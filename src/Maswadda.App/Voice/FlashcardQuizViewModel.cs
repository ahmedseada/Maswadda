using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Study;
using Maswadda.Application.Voice;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.Voice;

/// <summary>
/// The oral flashcard quiz (L4.13): makes flashcards from cards, then asks each question aloud (local TTS), takes the
/// answer by voice or typing, marks it (by meaning, optional AI judge; the user marks it when no model can), shows the correct answer and why, and
/// schedules the next review with SM-2. Scopes: this pad, the selected cards, or cards due across pads.
/// </summary>
public sealed class FlashcardQuizViewModel : ObservableObject
{
    private static readonly TimeSpan MaxAnswerRecording = TimeSpan.FromSeconds(25);

    private readonly BoardViewModel _board;
    private readonly FlashcardDeckService _deck;
    private readonly SpeechPlaybackService _player;
    private readonly IVoiceInput _voiceInput;
    private readonly KnownVoiceReadiness _readiness;
    private VoiceInputAvailability _listening = new(false, "Checking the microphone and the speech model…");
    private readonly INotificationCenter _notifications;
    private readonly ILogger<FlashcardQuizViewModel> _logger;

    private List<StudyFlashcard> _session = [];
    private int _index = -1;
    private FlashcardReviewState? _stateBeforeAnswer;
    private CancellationTokenSource? _speechCts;
    private CancellationTokenSource? _listenCts;
    private bool _isOpen;
    private bool _isBusy;
    private string _scopeLabel = string.Empty;
    private string _answerText = string.Empty;
    private bool _isListening;
    private AnswerScore? _result;
    private string _notice = string.Empty;
    private string _nextReviewText = string.Empty;
    private DeckSummary _summary = DeckSummary.Empty;
    private bool _readQuestionsAloud = true;
    private bool _useAiJudge;
    private bool _writeQuestionsWithAi;
    private bool _isFinished;
    private int _correctCount;
    private int _answeredCount;
    private StudyScope? _scope;

    public FlashcardQuizViewModel(
        BoardViewModel board,
        FlashcardDeckService deck,
        SpeechPlaybackService player,
        IVoiceInput voiceInput,
        IVoiceStudyReadinessPort readiness,
        INotificationCenter notifications,
        ILogger<FlashcardQuizViewModel> logger)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _deck = deck ?? throw new ArgumentNullException(nameof(deck));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _voiceInput = voiceInput ?? throw new ArgumentNullException(nameof(voiceInput));
        _readiness = new KnownVoiceReadiness(readiness ?? throw new ArgumentNullException(nameof(readiness)));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        CheckAnswerCommand = new AsyncRelayCommand(CheckAnswerAsync, () => HasQuestion && !HasResult && !IsBusy && !IsListening, ex => Fault("Check answer", ex));
        ToggleListenCommand = new AsyncRelayCommand(ToggleListenAsync, () => HasQuestion && !HasResult && !IsBusy, ex => Fault("Voice answer", ex), allowReentrancy: true);
        ReplayQuestionCommand = new AsyncRelayCommand(() => SpeakAsync(CurrentPrompt, CurrentLanguage), () => HasQuestion, ex => Fault("Read question", ex));
        ReadAnswerCommand = new AsyncRelayCommand(() => SpeakAsync(Current?.Card.Answer ?? string.Empty, CurrentLanguage), () => HasResult, ex => Fault("Read answer", ex));
        RevealCommand = new AsyncRelayCommand(RevealAsync, () => HasQuestion && !HasResult && !IsBusy, ex => Fault("Show answer", ex));
        NextCommand = new AsyncRelayCommand(NextAsync, () => HasResult, ex => Fault("Next flashcard", ex));
        MarkCorrectCommand = new AsyncRelayCommand(() => OverrideAsync(correct: true), () => HasResult, ex => Fault("Mark correct", ex));
        MarkWrongCommand = new AsyncRelayCommand(() => OverrideAsync(correct: false), () => HasResult, ex => Fault("Mark wrong", ex));
        CloseCommand = new RelayCommand(Close, onError: ex => Fault("Close quiz", ex));
        StartPadCommand = new AsyncRelayCommand(() => OpenAsync(StudyScopeKind.Pad), () => HasActivePad && !IsBusy, ex => Fault("Quiz this pad", ex));
        StartSelectionCommand = new AsyncRelayCommand(() => OpenForSelectionAsync(null), () => HasSelection && !IsBusy, ex => Fault("Quiz selection", ex));
        StartDueCommand = new AsyncRelayCommand(() => OpenAsync(StudyScopeKind.DueAcrossPads), () => !IsBusy, ex => Fault("Quiz due cards", ex));
    }

    public ICommand CheckAnswerCommand { get; }
    public ICommand ToggleListenCommand { get; }
    public ICommand ReplayQuestionCommand { get; }
    public ICommand ReadAnswerCommand { get; }
    public ICommand RevealCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand MarkCorrectCommand { get; }
    public ICommand MarkWrongCommand { get; }
    public ICommand CloseCommand { get; }
    public ICommand StartPadCommand { get; }
    public ICommand StartSelectionCommand { get; }
    public ICommand StartDueCommand { get; }

    public bool HasActivePad => _board.ActiveBoard is not null;

    public bool HasSelection => _board.ActiveBoard is not null && (_board.PrimarySelectedItem is not null || _board.Items.Any(i => i.IsSelected));

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value, Requery);
    }

    public string ScopeLabel
    {
        get => _scopeLabel;
        private set => SetProperty(ref _scopeLabel, value);
    }

    public DeckSummary Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value, () =>
        {
            OnPropertyChanged(nameof(DueTodayText));
            OnPropertyChanged(nameof(MasteredText));
            OnPropertyChanged(nameof(TotalText));
        });
    }

    public string DueTodayText => $"{Summary.DueToday} due today";
    public string MasteredText => $"{Summary.Mastered} mastered";
    public string TotalText => $"{Summary.Total} cards ({Summary.New} new)";

    public StudyFlashcard? Current => _index >= 0 && _index < _session.Count ? _session[_index] : null;

    public bool HasQuestion => Current is not null && !IsFinished;

    public string CurrentPrompt => Current is null ? string.Empty : FlashcardExtractor.PromptFor(Current.Card);

    public string CurrentLanguage => Current?.Card.Language ?? SpokenLanguage.English;

    public FlowDirection QuestionDirection => SpokenLanguage.IsArabic(CurrentLanguage) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;

    public string SourceLabel => Current is null ? string.Empty : $"From “{Current.Card.SourceTitle ?? "card"}” · {OriginLabel(Current.Card.Origin)}";

    public string ProgressText => _session.Count == 0 ? string.Empty : $"{Math.Min(_index + 1, _session.Count)} / {_session.Count}";

    public string AnswerText
    {
        get => _answerText;
        set => SetProperty(ref _answerText, value ?? string.Empty);
    }

    public bool IsListening
    {
        get => _isListening;
        private set => SetProperty(ref _isListening, value, () =>
        {
            OnPropertyChanged(nameof(ListenButtonLabel));
            Requery();
        });
    }

    public string ListenButtonLabel => IsListening ? "■ Stop & check" : "🎤 Answer by voice";

    public string ListenTooltip
    {
        get
        {
            VoiceInputAvailability availability = _listening;
            return availability.CanListen
                ? $"Say your answer, then click again to stop and check (stops by itself after {MaxAnswerRecording.TotalSeconds:0} s). {availability.Message}"
                : availability.Message;
        }
    }

    public bool CanUseVoice => _listening.CanListen;

    public AnswerScore? Result
    {
        get => _result;
        private set => SetProperty(ref _result, value, () =>
        {
            OnPropertyChanged(nameof(HasResult));
            OnPropertyChanged(nameof(VerdictText));
            OnPropertyChanged(nameof(IsCorrect));
            OnPropertyChanged(nameof(IsPartial));
            OnPropertyChanged(nameof(IsUnmarked));
            OnPropertyChanged(nameof(CorrectAnswerText));
            OnPropertyChanged(nameof(ExplanationText));
            OnPropertyChanged(nameof(JudgeNoteText));
            OnPropertyChanged(nameof(HasJudgeNote));
            Requery();
        });
    }

    public bool HasResult => Result is not null;
    public bool IsCorrect => Result?.Verdict == AnswerVerdict.Correct;
    public bool IsPartial => Result?.Verdict == AnswerVerdict.Partial;

    /// <summary>No model could mark the answer: "I was right" / "I was wrong" does.</summary>
    public bool IsUnmarked => Result?.Verdict == AnswerVerdict.Unmarked;

    public string VerdictText => Result is null ? string.Empty : Result.Verdict switch
    {
        AnswerVerdict.Correct => "✓ Correct",
        AnswerVerdict.Partial => "◐ Partly correct",
        AnswerVerdict.Unmarked => "Mark it yourself",
        _ => "✗ Not quite"
    };

    public string CorrectAnswerText => Current?.Card.Answer ?? string.Empty;
    public string ExplanationText => Result?.Explanation ?? string.Empty;
    public string JudgeNoteText => Result?.JudgeNote is { } note ? $"AI judge: {note}" : string.Empty;
    public bool HasJudgeNote => Result?.JudgeNote is not null;

    public string NextReviewText
    {
        get => _nextReviewText;
        private set => SetProperty(ref _nextReviewText, value);
    }

    /// <summary>A message above the question (what "Make flashcards" did, why a capability can't run, an empty deck).</summary>
    public string Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value, () => OnPropertyChanged(nameof(HasNotice)));
    }

    public bool HasNotice => Notice.Length > 0;

    public bool IsFinished
    {
        get => _isFinished;
        private set => SetProperty(ref _isFinished, value, () =>
        {
            OnPropertyChanged(nameof(HasQuestion));
            OnPropertyChanged(nameof(FinishedText));
            Requery();
        });
    }

    public string FinishedText => _answeredCount == 0
        ? "No questions answered."
        : $"Session done: {_correctCount} of {_answeredCount} correct. {Summary.DueToday} card(s) still due today.";

    public bool ReadQuestionsAloud
    {
        get => _readQuestionsAloud;
        set => SetProperty(ref _readQuestionsAloud, value, () =>
        {
            if (!value)
            {
                _player.Stop();
            }
        });
    }

    public string ReadAloudTooltip
    {
        get
        {
            CapabilityReadiness ar = _readiness[VoiceStudyCapability.ReadAloudArabic];
            CapabilityReadiness en = _readiness[VoiceStudyCapability.ReadAloudEnglish];
            return $"Read each question aloud with the local voice.\n{en.Tooltip}\n{ar.Tooltip}";
        }
    }

    public bool UseAiJudge
    {
        get => _useAiJudge;
        set => SetProperty(ref _useAiJudge, value);
    }

    public bool CanUseAiJudge => _readiness[VoiceStudyCapability.AnswerJudge].CanRun;

    public string JudgeTooltip => $"Let the chat model mark each answer (slower; a larger model judges better). {_readiness[VoiceStudyCapability.AnswerJudge].Tooltip}";

    public bool WriteQuestionsWithAi
    {
        get => _writeQuestionsWithAi;
        set => SetProperty(ref _writeQuestionsWithAi, value);
    }

    public bool CanWriteQuestionsWithAi => _readiness[VoiceStudyCapability.QuestionWriter].CanRun;

    public string WriteQuestionsTooltip => $"For cards without Q/A lines, term — definition rows or tables, let the tiny chat model write questions. {_readiness[VoiceStudyCapability.QuestionWriter].Tooltip}";

    public string ScoringTooltip
    {
        get
        {
            CapabilityReadiness meaning = _readiness[VoiceStudyCapability.AnswerMeaning];
            return $"Answers are marked by meaning: a similarity of {AnswerScorer.CorrectThreshold:P0} counts as correct, {AnswerScorer.PartialThreshold:P0} as partly correct. {meaning.Tooltip}";
        }
    }

    /// <summary>Makes flashcards from <paramref name="card"/> (or the selection) and opens the quiz on them.</summary>
    public async Task MakeFlashcardsFromSelectionAsync(CanvasItemViewModel? card)
    {
        IReadOnlyList<CardContent> cards = SelectedCards(card);
        if (cards.Count == 0)
        {
            _notifications.Publish("Make flashcards", "Select one or more cards first.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        await OpenWithCardsAsync(cards, $"{cards.Count} selected card(s)").ConfigureAwait(true);
    }

    /// <summary>Opens the quiz on <paramref name="card"/> (or the selection).</summary>
    public Task OpenForSelectionAsync(CanvasItemViewModel? card)
    {
        IReadOnlyList<CardContent> cards = SelectedCards(card);
        if (cards.Count == 0)
        {
            _notifications.Publish("Quiz", "Select one or more cards first, or quiz the whole pad.", ToastSeverity.Info, NotificationCategory.Feature);
            return Task.CompletedTask;
        }

        return OpenWithCardsAsync(cards, cards.Count == 1 ? $"“{cards[0].Title}”" : $"{cards.Count} selected cards");
    }

    /// <summary>Opens the quiz on this pad or on cards due across pads.</summary>
    public async Task OpenAsync(StudyScopeKind kind)
    {
        if (kind == StudyScopeKind.DueAcrossPads)
        {
            await StartSessionAsync(StudyScope.DueEverywhere, "Due today across all pads", build: null).ConfigureAwait(true);
            return;
        }

        if (_board.ActiveBoard is null)
        {
            _notifications.Publish("Quiz", "Open a pad first.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        IReadOnlyList<CardContent> cards = VoiceCardSnapshots.FromBoard(_board);
        await StartSessionAsync(StudyScope.Pad(_board.ActiveBoard.Id), $"This pad: {_board.BoardTitle}", cards).ConfigureAwait(true);
    }

    private Task OpenWithCardsAsync(IReadOnlyList<CardContent> cards, string label) =>
        StartSessionAsync(StudyScope.Cards(_board.ActiveBoard!.Id, cards.Select(c => c.Id).ToList()), label, cards);

    private async Task StartSessionAsync(StudyScope scope, string label, IReadOnlyList<CardContent>? build)
    {
        StopSpeechAndListening();
        _scope = scope;
        IsOpen = true;
        IsFinished = false;
        IsBusy = true;
        ScopeLabel = label;
        Notice = string.Empty;
        Result = null;
        AnswerText = string.Empty;
        _session = [];
        _index = -1;
        _correctCount = 0;
        _answeredCount = 0;
        NotifyQuestionChanged();
        _ = RefreshReadinessAsync();
        try
        {
            var notes = new List<string>();
            if (build is not null)
            {
                FlashcardBuildResult made = await _deck.BuildAsync(build, WriteQuestionsWithAi).ConfigureAwait(true);
                if (made.Added > 0 || made.Generated > 0)
                {
                    notes.Add($"Made {made.Added} new flashcard(s){(made.Generated > 0 ? $", {made.Generated} written by AI" : string.Empty)}; {made.Total} in this set.");
                }

                notes.AddRange(made.Notes);
            }

            HashSet<Guid>? live = scope.Kind == StudyScopeKind.DueAcrossPads ? null : _board.Items.Select(i => i.Id).ToHashSet();
            _session = (await _deck.LoadSessionAsync(scope, live).ConfigureAwait(true)).ToList();
            Summary = await _deck.GetSummaryAsync(scope.Kind == StudyScopeKind.DueAcrossPads ? null : scope.BoardId).ConfigureAwait(true);

            if (_session.Count == 0)
            {
                notes.Add(scope.Kind == StudyScopeKind.DueAcrossPads
                    ? "Nothing is due today. Make flashcards from a pad or a selection first."
                    : "No flashcards yet. Add \"Q: … / A: …\" lines, \"term — definition\" rows, a two-column table or a tree outline, or turn on \"Write questions with AI\" and try again.");
            }

            Notice = string.Join(' ', notes);
            if (_session.Count > 0)
            {
                await ShowQuestionAsync(0).ConfigureAwait(true);
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ShowQuestionAsync(int index)
    {
        _index = index;
        Result = null;
        AnswerText = string.Empty;
        NextReviewText = string.Empty;
        _stateBeforeAnswer = Current?.State;
        NotifyQuestionChanged();
        if (ReadQuestionsAloud && Current is not null)
        {
            await SpeakAsync(CurrentPrompt, CurrentLanguage).ConfigureAwait(true);
        }
    }

    private async Task CheckAnswerAsync()
    {
        if (Current is not { } card)
        {
            return;
        }

        StopSpeechAndListening();
        IsBusy = true;
        try
        {
            AnswerScore score = await _deck.ScoreAsync(card.Card, AnswerText, UseAiJudge && (await _readiness.CheckAsync(VoiceStudyCapability.AnswerJudge)).CanRun).ConfigureAwait(true);
            if (score.Verdict != AnswerVerdict.Unmarked)
            {
                await RecordAsync(card, AnswerScorer.ToQuality(score.Verdict), score.Similarity).ConfigureAwait(true);
                _answeredCount++;
                _correctCount += score.Verdict == AnswerVerdict.Correct ? 1 : 0;
            }

            Result = score;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task RevealAsync()
    {
        if (Current is not { } card)
        {
            return;
        }

        StopSpeechAndListening();
        AnswerScore score = AnswerScorer.Score(card.Card.Answer, null, null, card.Card.Language);
        await RecordAsync(card, 0, 0).ConfigureAwait(true);
        _answeredCount++;
        Result = score with { Explanation = SpokenLanguage.IsArabic(card.Card.Language) ? "هذه هي الإجابة؛ ستعود البطاقة غدًا." : "Here is the answer; this card comes back tomorrow." };
    }

    private async Task OverrideAsync(bool correct)
    {
        if (Current is not { } card || Result is null)
        {
            return;
        }

        bool wasCorrect = Result.Verdict == AnswerVerdict.Correct;
        _answeredCount += IsUnmarked ? 1 : 0;
        // Re-grade from the state before this answer so the override replaces the automatic grade.
        StudyFlashcard original = card with { State = _stateBeforeAnswer ?? card.State };
        await RecordAsync(original, AnswerScorer.ToQuality(correct ? AnswerVerdict.Correct : AnswerVerdict.Incorrect), correct ? 1.0 : 0.0).ConfigureAwait(true);
        if (correct != wasCorrect)
        {
            _correctCount += correct ? 1 : -1;
        }

        Result = Result with
        {
            Verdict = correct ? AnswerVerdict.Correct : AnswerVerdict.Incorrect,
            Explanation = correct ? "Marked correct by you." : "Marked wrong by you."
        };
    }

    private async Task RecordAsync(StudyFlashcard card, int quality, double? score)
    {
        FlashcardReviewState next = await _deck.RecordAsync(card, quality, score).ConfigureAwait(true);
        _session[_index] = card with { State = next };
        NextReviewText = next.IntervalDays <= 1
            ? "Next review: tomorrow"
            : $"Next review in {next.IntervalDays} days{(SpacedRepetition.IsMastered(next) ? " · mastered" : string.Empty)}";
    }

    private async Task NextAsync()
    {
        StopSpeechAndListening();
        if (_index + 1 < _session.Count)
        {
            await ShowQuestionAsync(_index + 1).ConfigureAwait(true);
            return;
        }

        Summary = await _deck.GetSummaryAsync(_scope?.Kind == StudyScopeKind.DueAcrossPads ? null : _scope?.BoardId).ConfigureAwait(true);
        IsFinished = true;
        Result = null;
        NotifyQuestionChanged();
    }

    private async Task ToggleListenAsync()
    {
        if (!IsListening)
        {
            VoiceInputAvailability availability = await Task.Run(_voiceInput.CheckAvailability);
            if (!availability.CanListen)
            {
                Notice = availability.Message;
                return;
            }

            _player.Stop();
            await _voiceInput.StartAsync().ConfigureAwait(true);
            IsListening = true;
            _listenCts = new CancellationTokenSource();
            _ = AutoStopListeningAsync(_listenCts.Token);
            return;
        }

        _listenCts?.Cancel();
        IsListening = false;
        IsBusy = true;
        AiResult<string> heard;
        try
        {
            heard = await _voiceInput.StopAndTranscribeAsync().ConfigureAwait(true);
        }
        finally
        {
            IsBusy = false;
        }

        if (!heard.IsSuccess)
        {
            Notice = heard.Message ?? "Voice answer failed. Type your answer instead.";
            return;
        }

        AnswerText = heard.Value!.Trim();
        await CheckAnswerAsync().ConfigureAwait(true);
    }

    private async Task AutoStopListeningAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(MaxAnswerRecording, ct).ConfigureAwait(true);
            if (IsListening)
            {
                await ToggleListenAsync().ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped by the user.
        }
    }

    private async Task SpeakAsync(string text, string language)
    {
        if (string.IsNullOrWhiteSpace(text) || Current is null)
        {
            return;
        }

        _speechCts?.Cancel();
        _speechCts = new CancellationTokenSource();
        CancellationToken ct = _speechCts.Token;
        CapabilityReadiness voice = await _readiness.CheckAsync(SpokenLanguage.IsArabic(language) ? VoiceStudyCapability.ReadAloudArabic : VoiceStudyCapability.ReadAloudEnglish);
        if (ct.IsCancellationRequested)
        {
            return; // another question was asked, or the quiz closed, during the check
        }

        if (!voice.CanRun)
        {
            if (!Notice.Contains(voice.Label, StringComparison.Ordinal))
            {
                Notice = $"{voice.Message} Questions are shown as text.".Trim();
            }

            return;
        }

        AiResult<string> read = await _player.ReadAloudAsync(SpeechTextNormalizer.Normalize(text, language), language, ct).ConfigureAwait(true);
        if (!read.IsSuccess && !ct.IsCancellationRequested && IsOpen)
        {
            Notice = $"Read aloud failed: {read.Message}";
        }
    }

    private void Close()
    {
        StopSpeechAndListening();
        IsOpen = false;
        _session = [];
        _index = -1;
        Result = null;
        NotifyQuestionChanged();
    }

    private void StopSpeechAndListening()
    {
        _speechCts?.Cancel();
        _player.Stop();
        if (IsListening)
        {
            _listenCts?.Cancel();
            IsListening = false;
            _ = _voiceInput.CancelAsync();
        }
    }

    private IReadOnlyList<CardContent> SelectedCards(CanvasItemViewModel? card)
    {
        if (_board.ActiveBoard is null)
        {
            return [];
        }

        Guid boardId = _board.ActiveBoard.Id;
        IEnumerable<CanvasItemViewModel> source = card is not null
            ? (card.IsSelected ? _board.GetSelectedItems() : [card])
            : _board.GetSelectedItems().DefaultIfEmpty(_board.PrimarySelectedItem).OfType<CanvasItemViewModel>();
        return source.Select(i => VoiceCardSnapshots.From(i, boardId)).Where(c => !c.IsSecret).ToList();
    }

    private void NotifyQuestionChanged()
    {
        OnPropertyChanged(nameof(Current));
        OnPropertyChanged(nameof(HasQuestion));
        OnPropertyChanged(nameof(CurrentPrompt));
        OnPropertyChanged(nameof(CurrentLanguage));
        OnPropertyChanged(nameof(QuestionDirection));
        OnPropertyChanged(nameof(SourceLabel));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(CorrectAnswerText));
        Requery();
    }

    private async Task RefreshReadinessAsync()
    {
        try
        {
            VoiceInputAvailability listening = await Task.Run(_voiceInput.CheckAvailability);
            if (await _readiness.RefreshAsync())
            {
                _listening = listening;
                RefreshReadinessProperties();
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fault("Check the voices", ex);
        }
    }

    private void RefreshReadinessProperties()
    {
        OnPropertyChanged(nameof(ListenTooltip));
        OnPropertyChanged(nameof(CanUseVoice));
        OnPropertyChanged(nameof(ReadAloudTooltip));
        OnPropertyChanged(nameof(CanUseAiJudge));
        OnPropertyChanged(nameof(JudgeTooltip));
        OnPropertyChanged(nameof(CanWriteQuestionsWithAi));
        OnPropertyChanged(nameof(WriteQuestionsTooltip));
        OnPropertyChanged(nameof(ScoringTooltip));
    }

    private void Requery() => NotifyCommands(
        CheckAnswerCommand, ToggleListenCommand, ReplayQuestionCommand, ReadAnswerCommand, RevealCommand, NextCommand,
        MarkCorrectCommand, MarkWrongCommand, StartPadCommand, StartSelectionCommand, StartDueCommand);

    private static string OriginLabel(FlashcardOrigin origin) => origin switch
    {
        FlashcardOrigin.QuestionAnswer => "Q/A",
        FlashcardOrigin.TermDefinition => "term — definition",
        FlashcardOrigin.TableRow => "table row",
        FlashcardOrigin.Outline => "outline",
        _ => "AI question"
    };

    private void Fault(string context, Exception ex)
    {
        _logger.LogError(ex, "{Context} failed.", context);
        _notifications.ReportCrash(context, ex);
    }
}
