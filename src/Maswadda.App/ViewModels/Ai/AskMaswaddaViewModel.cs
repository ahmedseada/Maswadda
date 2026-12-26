using System.Collections.ObjectModel;
using System.Windows.Input;
using Maswadda.Application.Ai.Commands;
using Maswadda.Application.CardGraph;
using Maswadda.Application.Ports;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Maswadda.App.ViewModels.Ai;

/// <summary>One step of the preview: its summary, the exact changes, or the problem that stops it.</summary>
public sealed record AskMaswaddaStepRow(string Summary, IReadOnlyList<string> Changes, string? Problem)
{
    public bool HasProblem => Problem is not null;

    public int ChangeCount => Changes.Count;
}

/// <summary>Tone of the message line in the Ask Maswadda panel.</summary>
public enum AskMaswaddaMessageKind
{
    None = 0,
    Info = 1,
    Question = 2,
    Refusal = 3,
    Success = 4,
    Error = 5
}

/// <summary>
/// Ask Maswadda (S-D2): a mode of Quick Open that turns a natural-language request into a previewed, undoable
/// command plan over the app's fixed action set. A chat model makes the plan; the panel shows exactly what will
/// change, runs it on Run, and undoes the whole run as one step.
/// </summary>
public sealed class AskMaswaddaViewModel : ObservableObject
{
    private readonly BoardCommandPlanner _planner;
    private AiTextModelStatus _modelStatus = AiTextModelStatus.Unavailable("Checking which model can read your request…"); // the last known one
    private readonly BoardCommandExecutor _executor;
    private readonly IBoardCommandSurface _surface;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<AskMaswaddaViewModel> _logger;
    private readonly BoardViewModel? _board;

    private string _request = string.Empty;
    private string? _plannedRequest;
    private string? _chosenModel;
    private BoardCommandPreview? _preview;
    private bool _isBusy;
    private AnswerPreview? _live;
    private bool _thinkFirst = true;
    private string _message = string.Empty;
    private AskMaswaddaMessageKind _messageKind;
    private string? _note;
    private BoardCommandUndoEntry? _lastUndo;
    private string? _lastRunLabel;
    private CancellationTokenSource? _planCts;

    public AskMaswaddaViewModel(
        BoardCommandPlanner planner,
        BoardCommandExecutor executor,
        IBoardCommandSurface surface,
        INotificationCenter notifications,
        ILogger<AskMaswaddaViewModel>? logger = null,
        BoardViewModel? board = null,
        ChatModelListing? models = null)
    {
        _planner = planner;
        _executor = executor;
        _surface = surface;
        _notifications = notifications;
        _logger = logger ?? NullLogger<AskMaswaddaViewModel>.Instance;
        _board = board;
        ModelChoice = new ChatModelChoiceViewModel(models);
        ModelChoice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ChatModelChoiceViewModel.SelectedPath) && ModelChoice.SelectedPath != _chosenModel)
            {
                // Another model reads the request again.
                _chosenModel = ModelChoice.SelectedPath;
                _planCts?.Cancel();
                IsBusy = false;
                ClearResult();
                ShowExamples();
                OnPropertyChanged(nameof(IntroText));
            }
        };
        if (_board is not null)
        {
            _board.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName is nameof(BoardViewModel.CanUndo))
                {
                    OnPropertyChanged(nameof(CanUndo));
                    OnPropertyChanged(nameof(UndoLabel));
                    RefreshCommands();
                }
            };
        }

        PlanCommand = new AsyncRelayCommand(PlanAsync, () => !IsBusy && !string.IsNullOrWhiteSpace(Request), ex => Report("Ask Maswadda", ex));
        RunCommand = new AsyncRelayCommand(RunAsync, () => !IsBusy && CanRun, ex => Report("Ask Maswadda: Run", ex));
        CancelCommand = new RelayCommand(Cancel);
        UndoCommand = new AsyncRelayCommand(UndoAsync, () => !IsBusy && CanUndo, ex => Report("Ask Maswadda: Undo", ex));
        UseSuggestionCommand = new AsyncRelayCommand(p => UseSuggestionAsync(p as string), _ => !IsBusy, ex => Report("Ask Maswadda", ex));
    }

    /// <summary>Raised when the panel should close (Cancel with nothing to cancel).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>The model that reads this request.</summary>
    public ChatModelChoiceViewModel ModelChoice { get; }

    /// <summary>Lets a model that can reason do so before it plans. On at first: it is right far more often, and takes longer.</summary>
    public bool ThinkFirst
    {
        get => _thinkFirst;
        set => SetProperty(ref _thinkFirst, value);
    }

    public ObservableCollection<AskMaswaddaStepRow> Steps { get; } = [];

    public ObservableCollection<string> Suggestions { get; } = [];

    public ICommand PlanCommand { get; }
    public ICommand RunCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand UndoCommand { get; }
    public ICommand UseSuggestionCommand { get; }

    public string Request
    {
        get => _request;
        set
        {
            if (SetProperty(ref _request, value ?? string.Empty))
            {
                OnPropertyChanged(nameof(IsPreviewStale));
                OnPropertyChanged(nameof(CanRun));
                OnPropertyChanged(nameof(ShowPreviewButton));
                RefreshCommands();
            }
        }
    }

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

    public bool HasPreview => _preview is not null;

    /// <summary>The request text changed since the preview was built: Enter plans again instead of running.</summary>
    public bool IsPreviewStale => _preview is not null && !string.Equals(_plannedRequest, Request.Trim(), StringComparison.Ordinal);

    public bool CanRun => _preview is { CanRun: true } && !IsPreviewStale;

    /// <summary>Preview is offered when there is no preview yet, or the request changed since the last one.</summary>
    public bool ShowPreviewButton => _preview is null || IsPreviewStale;

    public string RunLabel => _preview is { ChangeCount: > 0 } ? $"Run {_preview.ChangeCount} change(s)" : "Run";

    public string PreviewHeader => _preview is null
        ? string.Empty
        : _preview.CanRun
            ? $"This will make {_preview.ChangeCount} change(s). Nothing changes until you press Run."
            : "This can't run yet:";

    public string Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
            {
                OnPropertyChanged(nameof(HasMessage));
            }
        }
    }

    public bool HasMessage => !string.IsNullOrWhiteSpace(Message);

    public AskMaswaddaMessageKind MessageKind
    {
        get => _messageKind;
        private set => SetProperty(ref _messageKind, value);
    }

    /// <summary>Extra line: which model answered.</summary>
    public string? Note
    {
        get => _note;
        private set
        {
            if (SetProperty(ref _note, value))
            {
                OnPropertyChanged(nameof(HasNote));
            }
        }
    }

    public bool HasNote => !string.IsNullOrWhiteSpace(Note);

    public bool HasSuggestions => Suggestions.Count > 0;

    /// <summary>
    /// Undo is the pad's ONE history (Ctrl+Z): the panel's button is offered while this run is the newest step there.
    /// Without the board (tests), the run's own undo entry is used.
    /// </summary>
    public bool CanUndo => _board?.History is { } history
        ? _lastRunLabel is not null && history.CanUndo && history.UndoDescription == _lastRunLabel
        : _lastUndo is { IsUndone: false } && _surface.CaptureState()?.BoardId == _lastUndo.BoardId;

    public string UndoLabel => _board?.History is not null ? "Undo (Ctrl+Z)" : _lastUndo is null ? "Undo" : $"Undo {_lastUndo.ChangeCount} change(s)";

    /// <summary>Help text shown before the first request: the model status line and what Ask Maswadda can do.</summary>
    public string IntroText
    {
        get
        {
            AiTextModelStatus status = _modelStatus;
            string model = ModelChoice.SelectedPath is not null
                ? "The model you chose here reads your request, in English or Arabic."
                : status.CanRun
                    ? $"{status.ModelName} reads your request, in English or Arabic. A bigger model understands more: choose it here when it is installed."
                    : ModelChoice.HasChoice ? $"{status.Message} Or choose an installed model here." : status.Message;
            return "Describe a change to this pad. You'll see exactly what changes before anything happens, and you can undo it in one step.\n" + model;
        }
    }

    /// <summary>Resets the panel for a new request (Quick Open entering Ask mode).</summary>
    public void Begin(string request)
    {
        _planCts?.Cancel();
        ClearResult();
        Request = request;
        OnPropertyChanged(nameof(IntroText));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(UndoLabel));
        ShowExamples();
        _ = RefreshModelsAsync();
    }

    private async Task RefreshModelsAsync()
    {
        try
        {
            AiTextModelStatus status = await Task.Run(_planner.GetModelStatus);
            _modelStatus = status;
            OnPropertyChanged(nameof(IntroText));
            if (!IsBusy && !HasPreview && !HasMessage && !HasSuggestions)
            {
                ShowExamples();
            }

            await ModelChoice.RefreshAsync(status.CanRun ? status.ModelName : null);
            OnPropertyChanged(nameof(IntroText));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The installed models could not be listed for Ask Maswadda.");
        }
    }

    /// <summary>Enter: plan the request, or run it when the preview is current and runnable.</summary>
    public Task SubmitAsync() =>
        CanRun ? RunAsync() : PlanAsync();

    /// <summary>What the model reasons while it plans; the plan itself is not text to read.</summary>
    public AnswerPreview? Live
    {
        get => _live;
        private set => SetProperty(ref _live, value);
    }

    private async Task PlanAsync()
    {
        string request = Request.Trim();
        if (request.Length == 0 || IsBusy)
        {
            return;
        }

        _planCts?.Cancel();
        var cts = new CancellationTokenSource();
        _planCts = cts;
        ClearResult();
        IsBusy = true;
        Message = ThinkFirst ? "Planning… A model that thinks first can take a while." : "Planning…";
        MessageKind = AskMaswaddaMessageKind.Info;
        try
        {
            BoardCommandBoardState? board = _surface.CaptureState();
            if (board is null)
            {
                ShowMessage("Open a pad first.", AskMaswaddaMessageKind.Error);
                return;
            }

            Live = _board?.AnswerPreviews.InPlace(request);
            BoardCommandOutcome outcome = await _planner.PlanAsync(request, board, cts.Token, ModelChoice.SelectedPath, ThinkFirst, Live);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            Note = outcome.Note;
            switch (outcome.Kind)
            {
                case BoardCommandOutcomeKind.Plan when outcome.Plan is not null:
                    // Re-capture: the pad may have changed while the model was thinking.
                    BoardCommandBoardState current = _surface.CaptureState() ?? board;
                    ShowPreview(BoardCommandPreviewBuilder.Build(outcome.Plan, current), request);
                    break;
                case BoardCommandOutcomeKind.Rejected:
                    ShowMessage(outcome.Message, AskMaswaddaMessageKind.Refusal);
                    break;
                case BoardCommandOutcomeKind.NoModel:
                    ShowMessage(ModelChoice.HasChoice ? $"{outcome.Message} Or choose another installed model above." : outcome.Message, AskMaswaddaMessageKind.Error);
                    break;
                default:
                    ShowMessage(outcome.Message, AskMaswaddaMessageKind.Question);
                    ShowSuggestions(outcome.Suggestions);
                    break;
            }
        }
        finally
        {
            if (ReferenceEquals(_planCts, cts))
            {
                Live = null;
                IsBusy = false;
            }
        }
    }

    private async Task RunAsync()
    {
        if (_preview is not { CanRun: true } preview || IsPreviewStale)
        {
            return;
        }

        IsBusy = true;
        try
        {
            string label = $"Ask Maswadda: {preview.Plan.Request}";
            bool changesPadsOrFolders = preview.Operations.Any(o => o is CreateFolderOperation or MovePadOperation);
            BoardCommandRunResult result = _board?.History is null || changesPadsOrFolders
                ? await _executor.ExecuteAsync(preview, _surface)
                : await _board.RunAsOneStepAsync(label, () => _executor.ExecuteAsync(preview, _surface));
            _preview = null;
            Steps.Clear();
            RaisePreviewChanged();
            if (result.Succeeded)
            {
                if (_board?.History is null)
                {
                    _lastUndo = result.Undo;
                }
                else if (changesPadsOrFolders && result.Undo is { } undo)
                {
                    // Folder and pad changes are not card-graph changes: the run's own journal reverts them (undo only).
                    _board.RecordAsBoardOperation(new CanvasChangeSet(label, [], [], [], [])
                    {
                        Workspace = new CanvasWorkspaceStep("folder and pad changes made by Ask Maswadda can be undone but not redone.", null, ct => undo.UndoAsync(ct))
                    });
                }

                _lastRunLabel = label;
                ShowMessage($"{result.Message} Ctrl+Z reverts them all at once.", AskMaswaddaMessageKind.Success);
                _notifications.Publish("Ask Maswadda", $"{result.Message} ({preview.Plan.Request})", ToastSeverity.Success, NotificationCategory.Feature);
            }
            else
            {
                ShowMessage(result.Message, AskMaswaddaMessageKind.Error);
            }
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(UndoLabel));
            RefreshCommands();
        }
    }

    /// <summary>Undoes the last run (all of its changes) as one step.</summary>
    public async Task UndoAsync()
    {
        if (_board?.History is not null)
        {
            if (CanUndo)
            {
                await _board.UndoAsync();
            }

            OnPropertyChanged(nameof(CanUndo));
            RefreshCommands();
            return;
        }

        if (_lastUndo is not { } undo)
        {
            return;
        }

        IsBusy = true;
        try
        {
            bool undone = await undo.UndoAsync();
            ShowMessage(
                undone ? $"Undid {undo.ChangeCount} change(s)." : "That change can't be undone any more (the pad changed or it was already undone).",
                undone ? AskMaswaddaMessageKind.Success : AskMaswaddaMessageKind.Error);
            if (undone)
            {
                _notifications.Publish("Ask Maswadda", $"Undid: {undo.Label}", ToastSeverity.Info, NotificationCategory.Feature);
            }
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanUndo));
            OnPropertyChanged(nameof(UndoLabel));
            RefreshCommands();
        }
    }

    private async Task UseSuggestionAsync(string? suggestion)
    {
        if (string.IsNullOrWhiteSpace(suggestion))
        {
            return;
        }

        Request = suggestion;
        await PlanAsync();
    }

    private void Cancel()
    {
        _planCts?.Cancel();
        if (_preview is not null || HasMessage)
        {
            ClearResult();
            IsBusy = false;
            ShowExamples();
            return;
        }

        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ShowPreview(BoardCommandPreview preview, string request)
    {
        _preview = preview;
        _plannedRequest = request;
        Steps.Clear();
        foreach (BoardCommandStepPreview step in preview.Steps)
        {
            Steps.Add(new AskMaswaddaStepRow(step.Summary, step.Operations.Select(o => o.Description).ToList(), step.Problem));
        }

        if (!preview.CanRun)
        {
            MessageKind = AskMaswaddaMessageKind.Question;
            Message = preview.Problems.FirstOrDefault() ?? "Nothing would change.";
        }
        else
        {
            Message = string.Empty;
            MessageKind = AskMaswaddaMessageKind.None;
        }

        RaisePreviewChanged();
    }

    private void ShowMessage(string message, AskMaswaddaMessageKind kind)
    {
        Message = message;
        MessageKind = kind;
    }

    /// <summary>Examples are requests for a model, so they show only when one can read them.</summary>
    private void ShowExamples() =>
        ShowSuggestions(ModelChoice.SelectedPath is not null || _modelStatus.CanRun ? BoardCommandCatalog.ExamplePhrasings : []);

    private void ShowSuggestions(IReadOnlyList<string> suggestions)
    {
        Suggestions.Clear();
        foreach (string s in suggestions)
        {
            Suggestions.Add(s);
        }

        OnPropertyChanged(nameof(HasSuggestions));
    }

    private void ClearResult()
    {
        _preview = null;
        _plannedRequest = null;
        Steps.Clear();
        Message = string.Empty;
        MessageKind = AskMaswaddaMessageKind.None;
        Note = null;
        Suggestions.Clear();
        OnPropertyChanged(nameof(HasSuggestions));
        RaisePreviewChanged();
    }

    private void RaisePreviewChanged()
    {
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(IsPreviewStale));
        OnPropertyChanged(nameof(CanRun));
        OnPropertyChanged(nameof(ShowPreviewButton));
        OnPropertyChanged(nameof(RunLabel));
        OnPropertyChanged(nameof(PreviewHeader));
        RefreshCommands();
    }

    private void RefreshCommands() => NotifyCommands(PlanCommand, RunCommand, UndoCommand, UseSuggestionCommand);

    private void Report(string context, Exception ex)
    {
        _logger.LogError(ex, "{Context} failed.", context);
        IsBusy = false;
        ShowMessage($"Something went wrong: {ex.Message}", AskMaswaddaMessageKind.Error);
    }
}
