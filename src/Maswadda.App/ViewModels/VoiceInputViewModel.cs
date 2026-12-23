using System.Windows.Input;
using Maswadda.App.Services.Voice;
using Maswadda.Application.Models;
using Maswadda.Application.Ports;
using Maswadda.Application.Services.Voice;
using Microsoft.Extensions.Logging;

namespace Maswadda.App.ViewModels;

/// <summary>A text field dictation can insert into (the focused TextBox, wrapped by the VoiceDictation behaviour).</summary>
public interface IDictationTarget
{
    /// <summary>What the field is, for the indicator ("Quick Open", "Card text").</summary>
    string Name { get; }

    /// <summary>The control itself, to tell targets apart.</summary>
    object Identity { get; }

    /// <summary>False once the field is closed, hidden, disabled or read-only.</summary>
    bool IsAvailable { get; }

    /// <summary>Inserts a phrase at the caret (replacing the selection).</summary>
    void Insert(string phrase);
}

/// <summary>What the listening indicator is showing.</summary>
public enum VoiceIndicatorKind
{
    Hidden = 0,
    Listening = 1,
    Working = 2,
    Confirm = 3,
    Done = 4,
    Error = 5
}

/// <summary>
/// Voice input in the UI: the hotkey (push-to-talk or toggle), the mic buttons on text fields, voice commands with spoken
/// confirmations, and the compact listening indicator (level, live transcript, language, cancel). Every session runs on
/// the shared <see cref="IVoiceInputService"/>; this view model also follows sessions other features start (L2.14 live
/// dictation) so the indicator always shows when the microphone is open.
/// </summary>
public sealed class VoiceInputViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan DoneLinger = TimeSpan.FromSeconds(2.5);
    private static readonly TimeSpan ErrorLinger = TimeSpan.FromSeconds(12);

    private readonly IVoiceInputService _voice;
    private readonly IVoiceCommandRouter _router;
    private readonly ISettingsService _settings;
    private readonly IUiDeliveryBus _bus;
    private readonly INotificationCenter _notifications;
    private readonly ILogger<VoiceInputViewModel> _logger;

    private IVoiceSession? _shown;
    private IVoiceSession? _own;
    private VoiceSessionPurpose _purpose;
    private IDictationTarget? _target;
    private bool _startedByHotkey;
    private bool _pushToTalkHeld;
    private VoiceCommandOutcome? _pending;
    private int _confirmationAttempts;
    private int _insertedPhrases;
    private CancellationTokenSource? _lingerCts;

    private VoiceIndicatorKind _kind;
    private string _title = string.Empty;
    private string _detail = string.Empty;
    private string _partialText = string.Empty;
    private double _levelFraction;
    private double _peakFraction;
    private bool _isClipping;
    private string _languageLabel = string.Empty;
    private string _hotkeyText = VoiceHotkey.DefaultText;
    private int _disposed;

    public VoiceInputViewModel(
        IVoiceInputService voice,
        IVoiceCommandRouter router,
        ISettingsService settings,
        IUiDeliveryBus bus,
        INotificationCenter notifications,
        ILogger<VoiceInputViewModel> logger)
    {
        _voice = voice ?? throw new ArgumentNullException(nameof(voice));
        _router = router ?? throw new ArgumentNullException(nameof(router));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _bus = bus ?? throw new ArgumentNullException(nameof(bus));
        _notifications = notifications ?? throw new ArgumentNullException(nameof(notifications));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        CancelCommand = new RelayCommand(Cancel, onError: ReportFault);
        StopCommand = new RelayCommand(() => _ = _shown?.StopAsync(), () => _shown is not null, ReportFault);
        CycleLanguageCommand = new AsyncRelayCommand(CycleLanguageAsync, onError: ReportFault);
        ToggleVoiceCommandCommand = new RelayCommand(ToggleVoiceCommand, onError: ReportFault);
        ConfirmRunCommand = new AsyncRelayCommand(() => ResolveConfirmationAsync(run: true), () => _pending is not null, ReportFault);
        ConfirmCancelCommand = new AsyncRelayCommand(() => ResolveConfirmationAsync(run: false), () => _pending is not null, ReportFault);

        _voice.SessionStarted += OnSessionStarted;
        _settings.SettingsChanged += OnSettingsChanged;
        ApplySettings(_settings.Current);
    }

    /// <summary>Raised when dictation starts or stops, so mic buttons can show which field is listening.</summary>
    public event Action? DictationStateChanged;

    public ICommand CancelCommand { get; }

    public ICommand StopCommand { get; }

    public ICommand CycleLanguageCommand { get; }

    /// <summary>Toolbar/palette "Voice command": listen for one command (toggle).</summary>
    public ICommand ToggleVoiceCommandCommand { get; }

    public ICommand ConfirmRunCommand { get; }

    public ICommand ConfirmCancelCommand { get; }

    public VoiceIndicatorKind Kind
    {
        get => _kind;
        private set
        {
            if (SetProperty(ref _kind, value))
            {
                OnPropertyChanged(nameof(IsVisible));
                OnPropertyChanged(nameof(IsListening));
                OnPropertyChanged(nameof(IsConfirming));
                OnPropertyChanged(nameof(IsError));
                OnPropertyChanged(nameof(IsDone));
                OnPropertyChanged(nameof(IsWorking));
                OnPropertyChanged(nameof(ShowsLevel));
            }
        }
    }

    public bool IsVisible => _kind != VoiceIndicatorKind.Hidden;

    public bool IsListening => _kind == VoiceIndicatorKind.Listening;

    public bool IsWorking => _kind == VoiceIndicatorKind.Working;

    public bool IsConfirming => _kind == VoiceIndicatorKind.Confirm;

    public bool IsDone => _kind == VoiceIndicatorKind.Done;

    public bool IsError => _kind == VoiceIndicatorKind.Error;

    /// <summary>The level meter shows while the microphone is open.</summary>
    public bool ShowsLevel => _kind is VoiceIndicatorKind.Listening || (_kind == VoiceIndicatorKind.Confirm && _shown is not null);

    /// <summary>What is happening ("Dictating into Quick Open", "Voice command", "Run this?").</summary>
    public string Title
    {
        get => _title;
        private set => SetProperty(ref _title, value);
    }

    /// <summary>The hint, result or error under the title.</summary>
    public string Detail
    {
        get => _detail;
        private set => SetProperty(ref _detail, value);
    }

    /// <summary>The live transcript of the phrase being spoken.</summary>
    public string PartialText
    {
        get => _partialText;
        private set
        {
            if (SetProperty(ref _partialText, value))
            {
                OnPropertyChanged(nameof(HasPartialText));
            }
        }
    }

    public bool HasPartialText => !string.IsNullOrWhiteSpace(_partialText);

    public double LevelFraction
    {
        get => _levelFraction;
        private set => SetProperty(ref _levelFraction, value);
    }

    public double PeakFraction
    {
        get => _peakFraction;
        private set => SetProperty(ref _peakFraction, value);
    }

    public bool IsClipping
    {
        get => _isClipping;
        private set => SetProperty(ref _isClipping, value);
    }

    /// <summary>"Auto", "العربية" or "English" (and the detected language in Auto).</summary>
    public string LanguageLabel
    {
        get => _languageLabel;
        private set => SetProperty(ref _languageLabel, value);
    }

    public string HotkeyText
    {
        get => _hotkeyText;
        private set
        {
            if (SetProperty(ref _hotkeyText, value))
            {
                OnPropertyChanged(nameof(VoiceCommandTooltip));
            }
        }
    }

    public VoiceHotkey Hotkey { get; private set; } = VoiceHotkey.Default;

    /// <summary>Tooltip of the toolbar's voice command button.</summary>
    public string VoiceCommandTooltip =>
        $"Voice command: say a command (\"new note\", \"fit to screen\", \"ملاحظة جديدة\"). Click, or hold {HotkeyText} with no text field focused. Speech stays on this machine.";

    /// <summary>True while dictation is inserting into <paramref name="identity"/>.</summary>
    public bool IsDictatingInto(object identity) =>
        _own is not null && _purpose == VoiceSessionPurpose.Dictation && ReferenceEquals(_target?.Identity, identity);

    /// <summary>Why voice input cannot run, or null when it can (for disabled-button tooltips).</summary>
    public string? CantRunReason()
    {
        VoiceReadiness readiness = _voice.CheckReadiness();
        return readiness.CanRun ? null : readiness.Describe();
    }

    /// <summary>Mic button on a text field: start dictating into it, or stop when it is already listening.</summary>
    public async Task ToggleDictationAsync(IDictationTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (_own is { } running)
        {
            bool same = _purpose == VoiceSessionPurpose.Dictation && ReferenceEquals(_target?.Identity, target.Identity);
            await running.StopAsync();
            if (same)
            {
                return;
            }
        }

        Start(VoiceSessionPurpose.Dictation, target, byHotkey: false);
    }

    /// <summary>
    /// The voice hotkey went down. Dictates into <paramref name="focused"/> when a text field has focus, answers a pending
    /// "Run this?", and otherwise listens for a command. In toggle mode a second press finishes.
    /// </summary>
    public bool OnHotkeyDown(IDictationTarget? focused, bool isRepeat)
    {
        if (isRepeat)
        {
            return true;
        }

        bool pushToTalk = _settings.Current.VoiceActivationMode == VoiceActivationMode.PushToTalk;
        if (_own is { } running)
        {
            if (!pushToTalk)
            {
                _ = running.StopAsync();
            }

            return true;
        }

        if (_shown is not null)
        {
            ShowError($"Voice input is already listening ({VoiceText.Purpose(_shown.Options.Purpose)}). Stop it first.");
            return true;
        }

        _pushToTalkHeld = pushToTalk;
        if (_pending is not null)
        {
            Start(VoiceSessionPurpose.Confirmation, null, byHotkey: true);
        }
        else if (focused is { IsAvailable: true })
        {
            Start(VoiceSessionPurpose.Dictation, focused, byHotkey: true);
        }
        else if (_settings.Current.EnableVoiceCommands)
        {
            Start(VoiceSessionPurpose.Command, null, byHotkey: true);
        }
        else
        {
            _pushToTalkHeld = false;
            ShowError("Voice commands are off. Click into a text field to dictate, or turn voice commands on in Settings → Voice input.");
        }

        return true;
    }

    /// <summary>The voice hotkey (or one of its modifiers) went up: push-to-talk finishes the phrase.</summary>
    public void OnHotkeyUp()
    {
        if (!_pushToTalkHeld)
        {
            return;
        }

        _pushToTalkHeld = false;
        if (_own is { } running && _startedByHotkey)
        {
            _ = running.StopAsync();
        }
    }

    /// <summary>The window lost focus: a held push-to-talk key can no longer be released, so finish now.</summary>
    public void OnWindowDeactivated() => OnHotkeyUp();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _voice.SessionStarted -= OnSessionStarted;
        _settings.SettingsChanged -= OnSettingsChanged;
        _own?.Cancel();
        _lingerCts?.Cancel();
        _lingerCts?.Dispose();
    }

    /// <summary>Starts a session of ours; shows the reason and returns false when voice cannot run.</summary>
    internal bool Start(VoiceSessionPurpose purpose, IDictationTarget? target, bool byHotkey)
    {
        bool held = byHotkey && _settings.Current.VoiceActivationMode == VoiceActivationMode.PushToTalk;
        VoiceSessionOptions options = purpose switch
        {
            VoiceSessionPurpose.Dictation => new VoiceSessionOptions(
                purpose,
                NoSpeechTimeout: held ? null : TimeSpan.FromSeconds(20),
                MaxDuration: TimeSpan.FromMinutes(10),
                TargetName: target?.Name),
            VoiceSessionPurpose.Command => new VoiceSessionOptions(
                purpose,
                StopAfterFirstPhrase: !held,
                NoSpeechTimeout: held ? null : TimeSpan.FromSeconds(6),
                MaxDuration: TimeSpan.FromSeconds(30)),
            _ => new VoiceSessionOptions(
                purpose,
                StopAfterFirstPhrase: !held,
                NoSpeechTimeout: held ? null : TimeSpan.FromSeconds(6),
                MaxDuration: TimeSpan.FromSeconds(12),
                PartialTranscripts: false)
        };

        _purpose = purpose;
        _target = target;
        _startedByHotkey = byHotkey;
        AiResult<IVoiceSession> started = _voice.Start(options);
        if (!started.IsSuccess)
        {
            _pushToTalkHeld = false;
            _target = null;
            string reason = started.Message ?? "Voice input is not available.";
            ShowError(reason);
            _notifications.Publish("Voice input", reason, ToastSeverity.Warning, NotificationCategory.Feature);
            return false;
        }

        IVoiceSession session = started.Value!;
        _own = session;
        if (!ReferenceEquals(_shown, session))
        {
            Follow(session); // SessionStarted normally did this already
        }
        else
        {
            Detail = ListeningHint(session); // now that it is known to be ours (push-to-talk hint)
        }

        DictationStateChanged?.Invoke();
        _ = HandleOwnSessionAsync(session, purpose);
        return true;
    }

    private void OnSessionStarted(IVoiceSession session) => _ = _bus.RunOnUiAsync(() => Follow(session));

    private void Follow(IVoiceSession session)
    {
        if (ReferenceEquals(_shown, session) || session.State is VoiceSessionState.Completed or VoiceSessionState.Cancelled or VoiceSessionState.Failed)
        {
            return;
        }

        if (_shown is not null)
        {
            _shown.Updated -= OnSessionUpdated;
        }

        _shown = session;
        session.Updated += OnSessionUpdated;
        _lingerCts?.Cancel();
        PartialText = string.Empty;
        LevelFraction = 0;
        PeakFraction = 0;
        Title = TitleFor(session);
        Detail = ListeningHint(session);
        LanguageLabel = VoiceText.Language(session.Language);
        Kind = _pending is not null ? VoiceIndicatorKind.Confirm : VoiceIndicatorKind.Listening;
        OnPropertyChanged(nameof(ShowsLevel));
        ((RelayCommand)StopCommand).NotifyCanExecuteChanged();
        _ = session.Completion.ContinueWith(_ => _bus.RunOnUiAsync(() => Unfollow(session)), TaskScheduler.Default);
    }

    private void Unfollow(IVoiceSession session)
    {
        session.Updated -= OnSessionUpdated;
        if (!ReferenceEquals(_shown, session))
        {
            return;
        }

        _shown = null;
        LevelFraction = 0;
        PeakFraction = 0;
        IsClipping = false;
        OnPropertyChanged(nameof(ShowsLevel));
        ((RelayCommand)StopCommand).NotifyCanExecuteChanged();
        if (!ReferenceEquals(_own, session) && _kind is VoiceIndicatorKind.Listening or VoiceIndicatorKind.Working)
        {
            // Someone else's session (live dictation): it reports its own result.
            Hide();
        }
    }

    private void OnSessionUpdated(VoiceSessionUpdate update)
    {
        IVoiceSession? session = _shown;
        _ = _bus.RunOnUiAsync(() => Apply(session, update));
    }

    private void Apply(IVoiceSession? session, VoiceSessionUpdate update)
    {
        if (session is null || !ReferenceEquals(session, _shown))
        {
            return;
        }

        switch (update.Kind)
        {
            case VoiceUpdateKind.Level when update.Level is { } level:
                LevelFraction = level.RmsFraction;
                PeakFraction = level.PeakFraction;
                IsClipping = level.IsClipping;
                break;
            case VoiceUpdateKind.Partial:
                PartialText = update.Text ?? string.Empty;
                break;
            case VoiceUpdateKind.Phrase when update.Phrase is { } phrase:
                PartialText = string.Empty;
                if (session.Language == VoiceLanguage.Auto && phrase.Language is { Length: > 0 } detected)
                {
                    LanguageLabel = $"Auto · {detected}";
                }

                if (ReferenceEquals(session, _own) && _purpose == VoiceSessionPurpose.Dictation)
                {
                    InsertIntoTarget(phrase.Text);
                }
                else
                {
                    Detail = $"“{phrase.Text}”";
                }

                break;
            case VoiceUpdateKind.Error when !string.IsNullOrWhiteSpace(update.Message):
                Detail = update.Message!;
                break;
            case VoiceUpdateKind.State when update.State == VoiceSessionState.Finishing:
                if (_kind == VoiceIndicatorKind.Listening)
                {
                    Kind = VoiceIndicatorKind.Working;
                    Detail = "Transcribing…";
                }

                break;
        }
    }

    private async Task HandleOwnSessionAsync(IVoiceSession session, VoiceSessionPurpose purpose)
    {
        VoiceSessionResult result = await session.Completion.ConfigureAwait(false);
        await _bus.RunOnUiAsync(async () =>
        {
            Unfollow(session);
            if (ReferenceEquals(_own, session))
            {
                _own = null;
                _pushToTalkHeld = false;
                DictationStateChanged?.Invoke();
            }

            try
            {
                await OnOwnSessionEndedAsync(purpose, result);
            }
            catch (Exception ex)
            {
                ReportFault(ex);
            }
        }).ConfigureAwait(false);
    }

    private async Task OnOwnSessionEndedAsync(VoiceSessionPurpose purpose, VoiceSessionResult result)
    {
        switch (purpose)
        {
            case VoiceSessionPurpose.Dictation:
                int inserted = _insertedPhrases;
                _insertedPhrases = 0;
                _target = null;
                if (result.State == VoiceSessionState.Cancelled)
                {
                    Hide();
                }
                else if (result.State == VoiceSessionState.Failed || (inserted == 0 && result.Message is not null && result.Phrases.Count == 0))
                {
                    ShowError(result.Message ?? "Dictation stopped.");
                }
                else
                {
                    ShowDone(inserted == 1 ? "Inserted 1 phrase." : $"Inserted {inserted} phrases.");
                }

                break;

            case VoiceSessionPurpose.Command:
                if (result.State == VoiceSessionState.Cancelled)
                {
                    Hide();
                }
                else if (!result.HasText)
                {
                    ShowError(result.Message ?? "No command was heard.");
                }
                else
                {
                    await RouteAsync(result.Text);
                }

                break;

            case VoiceSessionPurpose.Confirmation:
                if (_pending is null || result.State == VoiceSessionState.Cancelled)
                {
                    break;
                }

                VoiceConfirmation answer = VoiceConfirmationParser.Parse(result.Text);
                if (answer != VoiceConfirmation.Unknown)
                {
                    await ResolveConfirmationAsync(answer == VoiceConfirmation.Yes);
                }
                else
                {
                    _confirmationAttempts++;
                    Kind = VoiceIndicatorKind.Confirm;
                    Detail = result.HasText
                        ? $"Heard “{result.Text}”. Say yes / نعم or no / لا, or click Run or Cancel."
                        : "Say yes / نعم or no / لا, or click Run or Cancel.";
                    if (_confirmationAttempts < 2 && _settings.Current.VoiceSpokenConfirmations)
                    {
                        Start(VoiceSessionPurpose.Confirmation, null, byHotkey: false);
                    }
                }

                break;
        }
    }

    private async Task RouteAsync(string text)
    {
        Kind = VoiceIndicatorKind.Working;
        Title = "Voice command";
        Detail = $"“{text}”";
        VoiceCommandOutcome outcome = await _router.RouteAsync(text);
        HandleOutcome(outcome);
    }

    private void HandleOutcome(VoiceCommandOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case VoiceCommandOutcomeKind.Executed:
                ShowDone($"✓ {outcome.Message}", $"“{outcome.Utterance}”");
                break;
            case VoiceCommandOutcomeKind.NeedsConfirmation:
                _pending = outcome;
                _confirmationAttempts = 0;
                NotifyConfirmCommands();
                Kind = VoiceIndicatorKind.Confirm;
                Title = outcome.Plan is { } plan && plan.Steps.Count > 0
                    ? $"{outcome.Message} ({plan.Steps.Count} step{(plan.Steps.Count == 1 ? string.Empty : "s")})"
                    : outcome.Message;
                Detail = _settings.Current.VoiceSpokenConfirmations
                    ? "Run it? Say yes / نعم or no / لا, or click Run or Cancel."
                    : "Run it? Click Run or Cancel.";
                if (_settings.Current.VoiceSpokenConfirmations)
                {
                    Start(VoiceSessionPurpose.Confirmation, null, byHotkey: false);
                }

                break;
            case VoiceCommandOutcomeKind.OpenedQuickOpen:
            case VoiceCommandOutcomeKind.Cancelled:
                ShowDone(outcome.Message, $"“{outcome.Utterance}”");
                break;
            default:
                ShowError(outcome.Message);
                break;
        }
    }

    private async Task ResolveConfirmationAsync(bool run)
    {
        VoiceCommandOutcome? pending = _pending;
        if (pending is null)
        {
            return;
        }

        _pending = null;
        NotifyConfirmCommands();
        if (_own is { } listening && _purpose == VoiceSessionPurpose.Confirmation)
        {
            listening.Cancel();
        }

        Kind = VoiceIndicatorKind.Working;
        Detail = run ? "Running…" : "Cancelling…";
        HandleOutcome(await _router.ConfirmAsync(pending, run));
    }

    private void InsertIntoTarget(string text)
    {
        if (_target is { IsAvailable: true } target)
        {
            try
            {
                target.Insert(text);
                _insertedPhrases++;
                Detail = $"“{text}”";
                return;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Dictation could not insert into {Target}.", target.Name);
            }
        }

        // The field closed while speaking: keep the words.
        _notifications.Publish("Dictation", $"The field was closed, so this was not inserted: “{text}”", ToastSeverity.Info, NotificationCategory.Feature);
    }

    private void ToggleVoiceCommand()
    {
        if (_own is { } running && _purpose == VoiceSessionPurpose.Command)
        {
            _ = running.StopAsync();
            return;
        }

        if (_own is not null || _shown is not null)
        {
            ShowError("Voice input is already listening. Stop it first.");
            return;
        }

        Start(VoiceSessionPurpose.Command, null, byHotkey: false);
    }

    private void Cancel()
    {
        if (_own is { } running)
        {
            running.Cancel();
        }
        else
        {
            _shown?.Cancel();
        }

        if (_pending is { } pending)
        {
            _pending = null;
            NotifyConfirmCommands();
            pending.Plan?.Cancel?.Invoke();
        }

        Hide();
    }

    private async Task CycleLanguageAsync()
    {
        AppSettings current = _settings.Current;
        VoiceLanguage next = current.VoiceLanguage switch
        {
            VoiceLanguage.Auto => VoiceLanguage.Arabic,
            VoiceLanguage.Arabic => VoiceLanguage.English,
            _ => VoiceLanguage.Auto
        };

        await _settings.SaveAsync(current with { VoiceLanguage = next });
        LanguageLabel = VoiceText.Language(next);
        if (_shown is not null)
        {
            Detail = "The new language applies from the next time you speak.";
        }
    }

    private void ShowDone(string message, string? detail = null)
    {
        Kind = VoiceIndicatorKind.Done;
        Title = message;
        Detail = detail ?? string.Empty;
        PartialText = string.Empty;
        HideLater(DoneLinger);
    }

    private void ShowError(string message)
    {
        Kind = VoiceIndicatorKind.Error;
        Title = "Voice input";
        Detail = message;
        PartialText = string.Empty;
        HideLater(ErrorLinger);
    }

    private void Hide()
    {
        if (_shown is not null || _pending is not null)
        {
            return;
        }

        _lingerCts?.Cancel();
        Kind = VoiceIndicatorKind.Hidden;
        PartialText = string.Empty;
    }

    private void HideLater(TimeSpan delay)
    {
        _lingerCts?.Cancel();
        _lingerCts?.Dispose();
        var cts = new CancellationTokenSource();
        _lingerCts = cts;
        _ = Task.Delay(delay, cts.Token).ContinueWith(
            t =>
            {
                if (!t.IsCanceled)
                {
                    _ = _bus.RunOnUiAsync(() =>
                    {
                        if (!cts.IsCancellationRequested && _kind is VoiceIndicatorKind.Done or VoiceIndicatorKind.Error)
                        {
                            Hide();
                        }
                    });
                }
            },
            TaskScheduler.Default);
    }

    private string TitleFor(IVoiceSession session) => session.Options.Purpose switch
    {
        VoiceSessionPurpose.Dictation => $"Dictating into {session.Options.TargetName ?? "the field"}",
        VoiceSessionPurpose.Command => "Voice command",
        VoiceSessionPurpose.Confirmation => _title,
        VoiceSessionPurpose.LiveCards => "Live dictation → cards",
        _ => "Listening"
    };

    private string ListeningHint(IVoiceSession session)
    {
        bool held = ReferenceEquals(session, _own) ? _pushToTalkHeld : false;
        return session.Options.Purpose switch
        {
            VoiceSessionPurpose.Confirmation => "Say yes / نعم or no / لا, or click Run or Cancel.",
            VoiceSessionPurpose.Command when held => $"Say a command, then release {HotkeyText}.",
            VoiceSessionPurpose.Command => "Say a command (\"new note\", \"ملاحظة جديدة\"); a pause ends it.",
            _ when held => $"Speak, then release {HotkeyText}.",
            VoiceSessionPurpose.LiveCards => "Each pause starts a new card. Click Stop to finish.",
            _ => "Speak; text goes in at the caret as you pause. Click the mic again or Stop to finish."
        };
    }

    private void OnSettingsChanged(AppSettings settings) => _ = _bus.RunOnUiAsync(() => ApplySettings(settings));

    private void ApplySettings(AppSettings settings)
    {
        Hotkey = VoiceHotkey.ParseOrDefault(settings.VoiceHotkey);
        HotkeyText = Hotkey.Display;
        if (_shown is null)
        {
            LanguageLabel = VoiceText.Language(settings.VoiceLanguage);
        }
    }

    private void NotifyConfirmCommands() => NotifyCommands(ConfirmRunCommand, ConfirmCancelCommand);

    private void ReportFault(Exception ex)
    {
        _logger.LogError(ex, "Voice input UI action failed.");
        _notifications.ReportCrash("Voice input", ex);
    }
}
