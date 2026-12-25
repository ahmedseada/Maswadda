using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Maswadda.App.ViewModels;
using Maswadda.Application.Ports;
using Maswadda.Application.Study;
using Maswadda.Application.Voice;
using Maswadda.Domain.ValueObjects;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Maswadda.App.Voice;

/// <summary>Live card snapshots for the voice features (what is on screen, including unsaved edits).</summary>
public static class VoiceCardSnapshots
{
    public static CardContent From(CanvasItemViewModel item, Guid boardId)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new CardContent(
            item.Id,
            boardId,
            item.ItemType,
            item.Title,
            item.TextContent,
            new CanvasRect(item.X, item.Y, Math.Max(1, item.Width), Math.Max(1, item.EffectiveHeight)),
            item.Model.CodeLanguage,
            item.OriginalFileName,
            item.AiContextText is null ? string.Empty : item.ToPlainText());
    }

    public static IReadOnlyList<CardContent> FromBoard(BoardViewModel board)
    {
        ArgumentNullException.ThrowIfNull(board);
        Guid boardId = board.ActiveBoard?.Id ?? Guid.Empty;
        return board.Items.Select(i => From(i, boardId)).ToList();
    }
}

/// <summary>A voice choice in the tour bar.</summary>
public sealed record TourVoiceOption(string Label, string? Language);

/// <summary>A speed choice in the tour bar.</summary>
public sealed record TourSpeedOption(string Label, float Rate);

/// <summary>
/// The narrated board tour (S-B7): plays a pad card by card in the shared reading order, panning and zooming to each card
/// and highlighting it while the local TTS reads it (per-card Arabic/English voice), with play/pause, next/previous,
/// speed, voice, skip types, one-line summaries of long cards, a silent captioned fallback when a voice can't run, and
/// export of the whole tour as one audio file with chapters.
/// </summary>
public sealed class NarratedTourViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan CameraMove = TimeSpan.FromMilliseconds(700);
    private static readonly TimeSpan PauseBetweenCards = TimeSpan.FromMilliseconds(450);

    private readonly BoardViewModel _board;
    private readonly SpeechPlaybackService _player;
    private readonly KnownVoiceReadiness _readiness;
    private readonly IAiTextAssistant? _chat;
    private readonly IAudioProcessingPort? _audioProcessing;
    private readonly IPcmAudioCodecPort? _audioCodec;
    private readonly ISubtitleWriterPort? _subtitles;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<NarratedTourViewModel> _logger;
    private readonly CameraAnimator _camera;
    private readonly Dictionary<int, Task<AiResult<SpeechClip>>> _clips = [];
    private readonly Dictionary<int, Task<string>> _spokenTexts = [];
    private readonly Dictionary<Guid, string> _voiceOverrides = [];

    private TourPlan _plan = new([], false);
    private Guid _boardId;
    private CameraView? _startView;
    private CancellationTokenSource? _runCts;
    private Size _viewport = new(1100, 720);
    private bool _isOpen;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _isPreparing;
    private bool _isOptionsOpen;
    private bool _isExporting;
    private int _currentIndex = -1;
    private string _caption = string.Empty;
    private string _statusText = string.Empty;
    private string _statusTooltip = string.Empty;
    private bool _isSilentStop;
    private Rect _highlight = Rect.Empty;
    private TourSpeedOption _selectedSpeed;
    private TourVoiceOption _selectedVoice;
    private bool _summarizeLongCards;
    private TourSkip _skip = TourSkip.None;

    public NarratedTourViewModel(
        BoardViewModel board,
        SpeechPlaybackService player,
        IVoiceStudyReadinessPort readiness,
        INotificationCenter notifications,
        ILogger<NarratedTourViewModel> logger,
        IAiTextAssistant? chat = null,
        IAudioProcessingPort? audioProcessing = null,
        IPcmAudioCodecPort? audioCodec = null,
        ISubtitleWriterPort? subtitles = null)
    {
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _readiness = new KnownVoiceReadiness(readiness ?? throw new ArgumentNullException(nameof(readiness)));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _chat = chat;
        _audioProcessing = audioProcessing;
        _audioCodec = audioCodec;
        _subtitles = subtitles;
        _camera = new CameraAnimator(board);

        SpeedOptions = [new("0.75×", 0.75f), new("1×", 1.0f), new("1.25×", 1.25f), new("1.5×", 1.5f), new("2×", 2.0f)];
        _selectedSpeed = SpeedOptions[1];
        VoiceOptions = [new("Auto-detect (Arabic / English)", null), new("Arabic voice", SpokenLanguage.Arabic), new("English voice", SpokenLanguage.English)];
        _selectedVoice = VoiceOptions[0];

        PlayPauseCommand = new RelayCommand(PlayPause, () => IsOpen && !_plan.IsEmpty, ex => Fault("Play / pause tour", ex));
        NextCommand = new RelayCommand(() => JumpTo(CurrentIndex + 1), () => IsOpen && CurrentIndex < _plan.Stops.Count - 1, ex => Fault("Next card", ex));
        PreviousCommand = new RelayCommand(() => JumpTo(CurrentIndex - 1), () => IsOpen && CurrentIndex > 0, ex => Fault("Previous card", ex));
        StopCommand = new RelayCommand(Stop, () => IsOpen, ex => Fault("Stop tour", ex));
        ToggleOptionsCommand = new RelayCommand(() => IsOptionsOpen = !IsOptionsOpen, onError: ex => Fault("Tour options", ex));
        CycleCardVoiceCommand = new RelayCommand(CycleCardVoice, () => CurrentStop is not null, ex => Fault("Card voice", ex));
        ExportAudioCommand = new AsyncRelayCommand(ExportAudioAsync, () => CanStart && !IsExporting, ex => Fault("Export narrated tour", ex));

        _board.ViewportChanged += OnViewportChanged;
        _board.PropertyChanged += OnBoardPropertyChanged;
    }

    public ObservableCollection<TourSpeedOption> SpeedOptions { get; }
    public ObservableCollection<TourVoiceOption> VoiceOptions { get; }

    public ICommand PlayPauseCommand { get; }
    public ICommand NextCommand { get; }
    public ICommand PreviousCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand ToggleOptionsCommand { get; }
    public ICommand CycleCardVoiceCommand { get; }
    public ICommand ExportAudioCommand { get; }

    /// <summary>A tour can start: a pad is open and has cards.</summary>
    public bool CanStart => _board.ActiveBoard is not null && _board.Items.Count > 0;

    public bool IsOpen
    {
        get => _isOpen;
        private set => SetProperty(ref _isOpen, value, Requery);
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set => SetProperty(ref _isPlaying, value, () => OnPropertyChanged(nameof(PlayPauseGlyph)));
    }

    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value, () =>
        {
            OnPropertyChanged(nameof(PlayPauseGlyph));
            OnPropertyChanged(nameof(PlayPauseTooltip));
        });
    }

    public string PlayPauseGlyph => IsPlaying && !IsPaused ? "⏸" : "▶";

    public string PlayPauseTooltip => IsPlaying && !IsPaused ? "Pause the tour (voice: \"pause\")" : "Play / resume the tour (voice: \"resume\")";

    public bool IsPreparing
    {
        get => _isPreparing;
        private set => SetProperty(ref _isPreparing, value);
    }

    public bool IsOptionsOpen
    {
        get => _isOptionsOpen;
        set => SetProperty(ref _isOptionsOpen, value);
    }

    public bool IsExporting
    {
        get => _isExporting;
        private set => SetProperty(ref _isExporting, value, Requery);
    }

    public int CurrentIndex
    {
        get => _currentIndex;
        private set => SetProperty(ref _currentIndex, value, () =>
        {
            OnPropertyChanged(nameof(CurrentStop));
            OnPropertyChanged(nameof(CurrentTitle));
            OnPropertyChanged(nameof(PositionText));
            OnPropertyChanged(nameof(CurrentVoiceLabel));
            OnPropertyChanged(nameof(CaptionDirection));
            Requery();
        });
    }

    public TourStop? CurrentStop => CurrentIndex >= 0 && CurrentIndex < _plan.Stops.Count ? _plan.Stops[CurrentIndex] : null;

    public string CurrentTitle => CurrentStop?.Title ?? "Narrated tour";

    public string PositionText => _plan.IsEmpty ? "0 / 0" : $"{Math.Max(0, CurrentIndex) + 1} / {_plan.Stops.Count}";

    public string Caption
    {
        get => _caption;
        private set => SetProperty(ref _caption, value);
    }

    public FlowDirection CaptionDirection => SpokenLanguage.IsArabic(CurrentStop is null ? null : LanguageFor(CurrentStop))
        ? FlowDirection.RightToLeft
        : FlowDirection.LeftToRight;

    /// <summary>The voice that reads the current card, as the card-voice button shows it.</summary>
    public string CurrentVoiceLabel => CurrentStop is null
        ? "Voice"
        : $"{SpokenLanguage.DisplayName(LanguageFor(CurrentStop))}{(_voiceOverrides.ContainsKey(CurrentStop.ItemId) ? " (this card)" : string.Empty)}";

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string StatusTooltip
    {
        get => _statusTooltip;
        private set => SetProperty(ref _statusTooltip, value);
    }

    /// <summary>The current card is shown as a caption only (its voice can't run here).</summary>
    public bool IsSilentStop
    {
        get => _isSilentStop;
        private set => SetProperty(ref _isSilentStop, value);
    }

    public bool HasHighlight => !_highlight.IsEmpty && IsOpen;
    public double HighlightLeft => _highlight.IsEmpty ? 0 : _highlight.X;
    public double HighlightTop => _highlight.IsEmpty ? 0 : _highlight.Y;
    public double HighlightWidth => _highlight.IsEmpty ? 0 : _highlight.Width;
    public double HighlightHeight => _highlight.IsEmpty ? 0 : _highlight.Height;

    public TourSpeedOption SelectedSpeed
    {
        get => _selectedSpeed;
        set => SetProperty(ref _selectedSpeed, value ?? SpeedOptions[1], InvalidateUpcoming);
    }

    public TourVoiceOption SelectedVoice
    {
        get => _selectedVoice;
        set => SetProperty(ref _selectedVoice, value ?? VoiceOptions[0], () =>
        {
            InvalidateUpcoming();
            OnPropertyChanged(nameof(CurrentVoiceLabel));
            OnPropertyChanged(nameof(CaptionDirection));
        });
    }

    /// <summary>Read long cards as a one-line summary (tiny chat model; a shortened text when it can't run).</summary>
    public bool SummarizeLongCards
    {
        get => _summarizeLongCards;
        set => SetProperty(ref _summarizeLongCards, value, InvalidateUpcoming);
    }

    public string SummarizeTooltip
    {
        get
        {
            CapabilityReadiness writer = _readiness[VoiceStudyCapability.QuestionWriter];
            return writer.CanRun
                ? $"Read cards longer than {TourOptions.DefaultLongCardCharacters} characters as a one-line AI summary. {writer.Message}"
                : $"Read cards longer than {TourOptions.DefaultLongCardCharacters} characters shortened to their first sentences. {writer.Tooltip}";
        }
    }

    public bool SkipMedia { get => _skip.HasFlag(TourSkip.Media); set => SetSkip(TourSkip.Media, value); }
    public bool SkipCode { get => _skip.HasFlag(TourSkip.Code); set => SetSkip(TourSkip.Code, value); }
    public bool SkipLinks { get => _skip.HasFlag(TourSkip.Links); set => SetSkip(TourSkip.Links, value); }
    public bool SkipShortcuts { get => _skip.HasFlag(TourSkip.Shortcuts); set => SetSkip(TourSkip.Shortcuts, value); }
    public bool SkipSectionHeadings { get => _skip.HasFlag(TourSkip.SectionHeadings); set => SetSkip(TourSkip.SectionHeadings, value); }
    public bool SkipTasks { get => _skip.HasFlag(TourSkip.Tasks); set => SetSkip(TourSkip.Tasks, value); }

    /// <summary>The canvas area's size (the overlay reports it), for framing cards.</summary>
    public void UpdateViewportSize(double width, double height)
    {
        if (width > 50 && height > 50)
        {
            _viewport = new Size(width, height);
            UpdateHighlight();
        }
    }

    /// <summary>Starts the tour of the open pad, from <paramref name="fromItemId"/> when given.</summary>
    public void StartForActivePad(Guid? fromItemId)
    {
        if (!CanStart)
        {
            _notifications.Publish("Narrated tour", "Open a pad with cards to play a tour.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        bool restart = IsOpen;
        CancelRun();
        if (!restart)
        {
            _startView = _camera.Current;
        }

        _boardId = _board.ActiveBoard!.Id;
        Replan();
        if (_plan.IsEmpty)
        {
            _notifications.Publish("Narrated tour", "Nothing to read on this pad: every card is skipped, empty or Secret.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        IsOpen = true;
        UpdateReadinessStatus();
        _ = RefreshReadinessAsync();
        StartRun(TourPlanner.IndexOf(_plan, fromItemId));
    }

    private void PlayPause()
    {
        if (!IsPlaying)
        {
            StartRun(Math.Max(0, CurrentIndex >= _plan.Stops.Count - 1 ? 0 : CurrentIndex));
            return;
        }

        if (IsPaused)
        {
            IsPaused = false;
            _player.Resume();
        }
        else
        {
            IsPaused = true;
            _player.Pause();
        }
    }

    private void JumpTo(int index)
    {
        if (_plan.IsEmpty)
        {
            return;
        }

        StartRun(Math.Clamp(index, 0, _plan.Stops.Count - 1));
    }

    private void Stop()
    {
        CancelRun();
        _player.Stop();
        IsOpen = false;
        IsOptionsOpen = false;
        IsPlaying = false;
        IsPaused = false;
        IsPreparing = false;
        SetHighlight(Rect.Empty);
        if (_startView is { } view)
        {
            _ = _camera.AnimateToAsync(view, _viewport, CameraMove, CancellationToken.None);
        }

        _startView = null;
        CurrentIndex = -1;
        Caption = string.Empty;
        _clips.Clear();
        _spokenTexts.Clear();
        _voiceOverrides.Clear();
    }

    private void StartRun(int index)
    {
        CancelRun();
        _runCts = new CancellationTokenSource();
        IsPaused = false;
        IsPlaying = true;
        _ = RunAsync(index, _runCts.Token);
    }

    private void CancelRun()
    {
        _runCts?.Cancel();
        _runCts?.Dispose();
        _runCts = null;
        _camera.Cancel();
        _player.Stop();
    }

    private async Task RunAsync(int startIndex, CancellationToken ct)
    {
        try
        {
            for (int i = startIndex; i < _plan.Stops.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                TourStop stop = _plan.Stops[i];
                CurrentIndex = i;
                Caption = stop.SpokenText;
                IsSilentStop = false;

                Task camera = MoveCameraToAsync(stop, ct);
                Task<AiResult<SpeechClip>> clipTask = ClipFor(i);
                if (i + 1 < _plan.Stops.Count)
                {
                    _ = ClipFor(i + 1); // prefetch the next card while this one plays
                }

                IsPreparing = !clipTask.IsCompleted;
                string spoken = await SpokenTextFor(i).ConfigureAwait(true);
                Caption = spoken;
                await camera.ConfigureAwait(true);
                AiResult<SpeechClip> clip = await clipTask.ConfigureAwait(true);
                IsPreparing = false;
                ct.ThrowIfCancellationRequested();

                if (clip.IsSuccess)
                {
                    await WaitWhilePausedAsync(ct).ConfigureAwait(true);
                    await _player.PlayAsync(clip.Value!, ct).ConfigureAwait(true);
                }
                else
                {
                    IsSilentStop = true;
                    StatusText = "Silent tour (captions)";
                    StatusTooltip = clip.Message ?? "Text-to-speech can't run here.";
                    await DelayWhileNotPausedAsync(ReadingTime(spoken), ct).ConfigureAwait(true);
                }

                ct.ThrowIfCancellationRequested();
                await DelayWhileNotPausedAsync(PauseBetweenCards, ct).ConfigureAwait(true);
            }

            IsPlaying = false;
            IsPreparing = false;
            StatusText = "Tour finished";
            StatusTooltip = "Press ▶ to play it again, or ■ to return to where you were.";
        }
        catch (OperationCanceledException)
        {
            // Jumped, stopped or switched pads.
        }
        catch (Exception ex)
        {
            IsPlaying = false;
            IsPreparing = false;
            Fault("Narrated tour", ex);
        }
    }

    private Task MoveCameraToAsync(TourStop stop, CancellationToken ct)
    {
        CanvasItemViewModel? item = _board.Items.FirstOrDefault(i => i.Id == stop.ItemId);
        if (item is null)
        {
            SetHighlight(Rect.Empty);
            return Task.CompletedTask;
        }

        var world = new Rect(item.X, item.Y, Math.Max(1, item.Width), Math.Max(1, item.EffectiveHeight));
        CameraView target = CameraAnimator.Frame(world, _viewport);
        UpdateHighlight();
        return _camera.AnimateToAsync(target, _viewport, CameraMove, ct);
    }

    private Task<AiResult<SpeechClip>> ClipFor(int index)
    {
        if (!_clips.TryGetValue(index, out Task<AiResult<SpeechClip>>? task))
        {
            task = SynthesizeAsync(index);
            _clips[index] = task;
        }

        return task;
    }

    private async Task<AiResult<SpeechClip>> SynthesizeAsync(int index)
    {
        TourStop stop = _plan.Stops[index];
        string language = LanguageFor(stop);
        CapabilityReadiness voice = await _readiness.CheckAsync(SpokenLanguage.IsArabic(language) ? VoiceStudyCapability.ReadAloudArabic : VoiceStudyCapability.ReadAloudEnglish);
        if (!voice.CanRun)
        {
            return AiResult<SpeechClip>.Fail(voice.Tooltip);
        }

        string text = await SpokenTextFor(index).ConfigureAwait(true);
        try
        {
            return await _player.PrepareAsync(_boardId, text, language, SelectedSpeed.Rate).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "Tour speech synthesis failed for {Card}.", stop.ItemId);
            return AiResult<SpeechClip>.Fail($"Text-to-speech failed: {ex.Message}");
        }
    }

    private Task<string> SpokenTextFor(int index)
    {
        if (!_spokenTexts.TryGetValue(index, out Task<string>? task))
        {
            task = BuildSpokenTextAsync(_plan.Stops[index]);
            _spokenTexts[index] = task;
        }

        return task;
    }

    private async Task<string> BuildSpokenTextAsync(TourStop stop)
    {
        string language = LanguageFor(stop);
        if (!SummarizeLongCards || !stop.IsLong)
        {
            return stop.SpokenText;
        }

        if (_chat is not null && (await _readiness.CheckAsync(VoiceStudyCapability.QuestionWriter)).CanRun)
        {
            try
            {
                AiResult<string> summary = await _chat.RewriteAsync(stop.SourceText, VoicePrompts.OneLineSummary).ConfigureAwait(true);
                if (summary.IsSuccess && !string.IsNullOrWhiteSpace(summary.Value))
                {
                    string head = string.IsNullOrWhiteSpace(stop.Title) ? string.Empty : stop.Title.Trim() + ". ";
                    return SpeechTextNormalizer.Normalize(head + summary.Value.Trim(), language);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _logger.LogDebug(ex, "One-line summary failed; shortening instead.");
            }
        }

        return TourPlanner.ShortenForSpeech(stop.SpokenText, language);
    }

    private string LanguageFor(TourStop stop) =>
        _voiceOverrides.TryGetValue(stop.ItemId, out string? forced) ? forced : SelectedVoice.Language ?? stop.Language;

    private void CycleCardVoice()
    {
        if (CurrentStop is not { } stop)
        {
            return;
        }

        // Detected → Arabic → English → detected.
        if (!_voiceOverrides.TryGetValue(stop.ItemId, out string? current))
        {
            _voiceOverrides[stop.ItemId] = SpokenLanguage.IsArabic(stop.Language) ? SpokenLanguage.English : SpokenLanguage.Arabic;
        }
        else if (current == (SpokenLanguage.IsArabic(stop.Language) ? SpokenLanguage.English : SpokenLanguage.Arabic))
        {
            _voiceOverrides[stop.ItemId] = stop.Language;
        }
        else
        {
            _voiceOverrides.Remove(stop.ItemId);
        }

        _clips.Remove(CurrentIndex);
        _spokenTexts.Remove(CurrentIndex);
        OnPropertyChanged(nameof(CurrentVoiceLabel));
        OnPropertyChanged(nameof(CaptionDirection));
        if (IsPlaying)
        {
            StartRun(CurrentIndex);
        }
    }

    private async Task WaitWhilePausedAsync(CancellationToken ct)
    {
        while (IsPaused)
        {
            await Task.Delay(120, ct).ConfigureAwait(true);
        }
    }

    private async Task DelayWhileNotPausedAsync(TimeSpan duration, CancellationToken ct)
    {
        TimeSpan remaining = duration;
        var step = TimeSpan.FromMilliseconds(100);
        while (remaining > TimeSpan.Zero)
        {
            await Task.Delay(step, ct).ConfigureAwait(true);
            if (!IsPaused)
            {
                remaining -= step;
            }
        }
    }

    private TimeSpan ReadingTime(string text)
    {
        int words = Math.Max(1, text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
        double seconds = Math.Clamp(words / (2.6 * SelectedSpeed.Rate), 2.0, 25.0);
        return TimeSpan.FromSeconds(seconds);
    }

    private void Replan()
    {
        _clips.Clear();
        _spokenTexts.Clear();
        _plan = TourPlanner.Build(VoiceCardSnapshots.FromBoard(_board), new TourOptions(_skip));
        OnPropertyChanged(nameof(PositionText));
    }

    private void SetSkip(TourSkip flag, bool on)
    {
        TourSkip next = on ? _skip | flag : _skip & ~flag;
        if (next == _skip)
        {
            return;
        }

        _skip = next;
        OnPropertyChanged(flag switch
        {
            TourSkip.Media => nameof(SkipMedia),
            TourSkip.Code => nameof(SkipCode),
            TourSkip.Links => nameof(SkipLinks),
            TourSkip.Shortcuts => nameof(SkipShortcuts),
            TourSkip.SectionHeadings => nameof(SkipSectionHeadings),
            _ => nameof(SkipTasks)
        });

        if (!IsOpen)
        {
            return;
        }

        Guid? current = CurrentStop?.ItemId;
        bool wasPlaying = IsPlaying && !IsPaused;
        CancelRun();
        Replan();
        if (_plan.IsEmpty)
        {
            Stop();
            _notifications.Publish("Narrated tour", "Every card is skipped now; the tour stopped.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        int index = TourPlanner.IndexOf(_plan, current);
        if (wasPlaying)
        {
            StartRun(index);
        }
        else
        {
            IsPlaying = false;
            CurrentIndex = index;
        }
    }

    private void InvalidateUpcoming()
    {
        foreach (int key in _clips.Keys.Where(k => k > CurrentIndex).ToList())
        {
            _clips.Remove(key);
        }

        foreach (int key in _spokenTexts.Keys.Where(k => k > CurrentIndex).ToList())
        {
            _spokenTexts.Remove(key);
        }

        if (IsOpen)
        {
            UpdateReadinessStatus();
        }
    }

    private async Task RefreshReadinessAsync()
    {
        try
        {
            if (await _readiness.RefreshAsync() && IsOpen)
            {
                UpdateReadinessStatus();
                OnPropertyChanged(nameof(SummarizeTooltip));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Fault("Check the voices", ex);
        }
    }

    private void UpdateReadinessStatus()
    {
        if (!_readiness.IsKnown)
        {
            StatusText = $"{_plan.Stops.Count} cards · checking the voices…";
            return;
        }

        bool needsArabic = _plan.Stops.Any(s => SpokenLanguage.IsArabic(LanguageFor(s)));
        bool needsEnglish = _plan.Stops.Any(s => !SpokenLanguage.IsArabic(LanguageFor(s)));
        var problems = new List<CapabilityReadiness>();
        var ok = new List<CapabilityReadiness>();
        foreach ((bool needed, VoiceStudyCapability capability) in new[] { (needsArabic, VoiceStudyCapability.ReadAloudArabic), (needsEnglish, VoiceStudyCapability.ReadAloudEnglish) })
        {
            if (!needed)
            {
                continue;
            }

            CapabilityReadiness r = _readiness[capability];
            (r.CanRun ? ok : problems).Add(r);
        }

        StatusText = problems.Count == 0
            ? $"{_plan.Stops.Count} cards · {(_plan.RightToLeft ? "right-to-left" : "left-to-right")} order"
            : ok.Count == 0 ? "Silent tour (captions): no voice can run" : $"Some cards silent: {string.Join(", ", problems.Select(p => p.Label))} can't run";
        StatusTooltip = string.Join("\n", ok.Concat(problems).Select(r => r.Tooltip).DefaultIfEmpty("Reading order: frames, then top-to-bottom rows."));
    }

    private void OnViewportChanged(object? sender, EventArgs e) => UpdateHighlight();

    private void OnBoardPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(BoardViewModel.ActiveBoard) && IsOpen && _board.ActiveBoard?.Id != _boardId)
        {
            _startView = null;
            Stop();
        }
    }

    private void UpdateHighlight()
    {
        if (!IsOpen || CurrentStop is not { } stop || _board.Items.FirstOrDefault(i => i.Id == stop.ItemId) is not { } item)
        {
            SetHighlight(Rect.Empty);
            return;
        }

        const double ring = 8;
        double zoom = _board.Zoom;
        SetHighlight(new Rect(
            (item.X * zoom) + _board.PanX - ring,
            (item.Y * zoom) + _board.PanY - ring,
            (Math.Max(1, item.Width) * zoom) + (ring * 2),
            (Math.Max(1, item.EffectiveHeight) * zoom) + (ring * 2)));
    }

    private void SetHighlight(Rect rect)
    {
        _highlight = rect;
        OnPropertyChanged(nameof(HasHighlight));
        OnPropertyChanged(nameof(HighlightLeft));
        OnPropertyChanged(nameof(HighlightTop));
        OnPropertyChanged(nameof(HighlightWidth));
        OnPropertyChanged(nameof(HighlightHeight));
    }

    private async Task ExportAudioAsync()
    {
        if (!CanStart)
        {
            return;
        }

        bool fresh = !IsOpen;
        if (fresh)
        {
            _boardId = _board.ActiveBoard!.Id;
            Replan();
        }

        if (_plan.IsEmpty)
        {
            _notifications.Publish("Export narrated tour", "Nothing to read on this pad.", ToastSeverity.Info, NotificationCategory.Feature);
            return;
        }

        if (_audioCodec is null || _subtitles is null)
        {
            _notifications.Publish("Export narrated tour", "Exporting the tour needs Idrak's audio tools, which this build does not have.", ToastSeverity.Warning, NotificationCategory.Feature);
            return;
        }

        var dialog = new SaveFileDialog
        {
            Title = "Export narrated tour",
            Filter = "MP3 audio with chapters (*.mp3)|*.mp3|WAV audio with chapter cues (*.wav)|*.wav",
            FileName = SafeFileName(_board.BoardTitle) + " - tour",
            AddExtension = true
        };
        if (dialog.ShowDialog() != true)
        {
            return;
        }

        IsExporting = true;
        var clips = new List<TourAudioClip>();
        var silent = new List<string>();
        try
        {
            for (int i = 0; i < _plan.Stops.Count; i++)
            {
                StatusText = $"Exporting {i + 1} / {_plan.Stops.Count}…";
                AiResult<SpeechClip> clip = await ClipFor(i).ConfigureAwait(true);
                if (clip.IsSuccess)
                {
                    clips.Add(new TourAudioClip(_plan.Stops[i].Title, await File.ReadAllBytesAsync(clip.Value!.FilePath).ConfigureAwait(true), clip.Value.Text));
                }
                else
                {
                    silent.Add(_plan.Stops[i].Title);
                }
            }

            if (clips.Count == 0)
            {
                CapabilityReadiness voice = await _readiness.CheckAsync(VoiceStudyCapability.ReadAloudEnglish);
                _notifications.Publish("Export narrated tour", $"No card could be read aloud. {voice.Tooltip}", ToastSeverity.Warning, NotificationCategory.Feature);
                return;
            }

            StitchedTourAudio stitched = TourAudioStitcher.Stitch(clips, _audioCodec);
            string path = dialog.FileName;
            string title = $"{_board.BoardTitle} — narrated tour";
            bool mp3 = string.Equals(Path.GetExtension(path), ".mp3", StringComparison.OrdinalIgnoreCase);
            string? warning = null;
            if (mp3)
            {
                warning = await WriteMp3Async(stitched, path, title).ConfigureAwait(true);
                if (warning is not null)
                {
                    path = Path.ChangeExtension(path, ".wav");
                    await File.WriteAllBytesAsync(path, stitched.ToWavWithChapters(_audioCodec)).ConfigureAwait(true);
                }
            }
            else
            {
                await File.WriteAllBytesAsync(path, stitched.ToWavWithChapters(_audioCodec)).ConfigureAwait(true);
            }

            string stem = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileNameWithoutExtension(path));
            await File.WriteAllTextAsync(stem + ".chapters.vtt", stitched.ToChaptersVtt(_subtitles)).ConfigureAwait(true);
            await File.WriteAllTextAsync(stem + ".vtt", stitched.ToSubtitlesVtt(_subtitles)).ConfigureAwait(true);

            string skipped = silent.Count == 0 ? string.Empty : $" {silent.Count} card(s) had no voice and were left out.";
            _notifications.Publish(
                "Narrated tour exported",
                $"{Path.GetFileName(path)}: {stitched.Chapters.Count} chapters, {stitched.Duration:mm\\:ss}, with .chapters.vtt and .vtt subtitles.{skipped}{(warning is null ? string.Empty : " " + warning)}",
                ToastSeverity.Success,
                NotificationCategory.Feature,
                path);
        }
        finally
        {
            IsExporting = false;
            if (IsOpen)
            {
                UpdateReadinessStatus();
            }
            else if (fresh)
            {
                StatusText = string.Empty;
            }
        }
    }

    /// <summary>Encodes MP3 through the L1.10 transcoder and puts ID3v2 chapters in front; returns a warning when MP3 isn't possible.</summary>
    private async Task<string?> WriteMp3Async(StitchedTourAudio stitched, string path, string title)
    {
        if (_audioProcessing is null)
        {
            return "MP3 encoding isn't available, so the tour was saved as WAV with chapter cues.";
        }

        string temp = Path.Combine(Path.GetTempPath(), "Maswadda", $"tour-{Guid.NewGuid():N}.wav");
        string tempMp3 = Path.ChangeExtension(temp, ".mp3");
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        try
        {
            await File.WriteAllBytesAsync(temp, _audioCodec!.EncodeWav(stitched.Audio)).ConfigureAwait(true);
            AiResult<string> encoded = await _audioProcessing.TranscodeAsync(temp, tempMp3, AudioExportFormat.Mp3).ConfigureAwait(true);
            if (!encoded.IsSuccess || !File.Exists(tempMp3))
            {
                return $"MP3 encoding failed ({encoded.Message}), so the tour was saved as WAV with chapter cues.";
            }

            // The MP3 encoder's fixed delay (1057 samples) shifts the sound; shift the chapters with it.
            TimeSpan delay = TimeSpan.FromSeconds(1057.0 / Math.Max(8000, stitched.Audio.SampleRate));
            byte[] tag = TourAudioStitcher.BuildId3ChapterTag(title, stitched.Chapters, delay);
            byte[] frames = await File.ReadAllBytesAsync(tempMp3).ConfigureAwait(true);
            await using FileStream output = File.Create(path);
            await output.WriteAsync(tag).ConfigureAwait(true);
            await output.WriteAsync(frames).ConfigureAwait(true);
            return null;
        }
        finally
        {
            TryDelete(temp);
            TryDelete(tempMp3);
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Temporary file; the OS cleans the temp folder.
        }
    }

    private static string SafeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        string clean = new(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(clean) ? "Pad" : clean.Trim();
    }

    private void Requery()
    {
        NotifyCommands(PlayPauseCommand, NextCommand, PreviousCommand, StopCommand, CycleCardVoiceCommand, ExportAudioCommand);
        OnPropertyChanged(nameof(HasHighlight));
    }

    private void Fault(string context, Exception ex)
    {
        _logger.LogError(ex, "{Context} failed.", context);
        _notifications.ReportCrash(context, ex);
    }

    public void Dispose()
    {
        CancelRun();
        _board.ViewportChanged -= OnViewportChanged;
        _board.PropertyChanged -= OnBoardPropertyChanged;
    }
}
